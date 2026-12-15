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
    const UMorphTarget* Target = Asset->FindMorphTargetAndIndex(Morph, Index);
    if (!Target || Asset->GetLODNum() != 3 || !Target->HasDataForLOD(0) ||
        !Target->HasDataForLOD(1) || !Target->HasDataForLOD(2))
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

    // 同じボーン姿勢を共有する撮影用メッシュ。視点だけを変える。
    Follower = NewObject<USkeletalMeshComponent>(Owner);
    Follower->SetupAttachment(Mesh);
    Follower->SetSkeletalMesh(Asset);
    Follower->SetCollisionEnabled(ECollisionEnabled::NoCollision);
    Follower->SetCastShadow(false);
    Follower->SetVisibleInSceneCaptureOnly(true);
    Follower->SetForcedLOD(1);
    Follower->RegisterComponent();
    Follower->SetLeaderPoseComponent(Mesh);
    Secondary = NewObject<UKakudollComponent>(Owner);
    Secondary->TargetMesh = Follower;
    Secondary->Profile = Profile;
    Secondary->HeadSocket = Driver->HeadSocket;
    Secondary->bIndependentFollowerView = true;
    Secondary->ViewCapture = NewObject<USceneCaptureComponent2D>(Owner);
    Secondary->ViewCapture->bCaptureEveryFrame = false;
    Secondary->ViewCapture->bCaptureOnMovement = false;
    Secondary->ViewCapture->RegisterComponent();
    Secondary->ViewCapture->SetWorldLocation(Driver->ViewCamera->GetComponentLocation());
    Secondary->RegisterComponent();

    // 入力用カメラとは別に同じ位置へ固定した正投影で、各メッシュの移動量を深度から測る。
    auto MakeProbe = [&](USkeletalMeshComponent* Subject)
    {
        USceneCaptureComponent2D* Probe = NewObject<USceneCaptureComponent2D>(Owner);
        Probe->bCaptureEveryFrame = false;
        Probe->bCaptureOnMovement = false;
        Probe->ProjectionType = ECameraProjectionMode::Orthographic;
        Probe->OrthoWidth = FMath::Max(10.f, static_cast<float>(Asset->GetBounds().BoxExtent.GetMax()) * 2.6f);
        Probe->CaptureSource = ESceneCaptureSource::SCS_SceneDepth;
        Probe->PrimitiveRenderMode = ESceneCapturePrimitiveRenderMode::PRM_UseShowOnlyList;
        Probe->ShowOnlyComponent(Subject);
        Probe->TextureTarget = NewObject<UTextureRenderTarget2D>(Probe);
        Probe->TextureTarget->InitCustomFormat(Side, Side, PF_FloatRGBA, true);
        Probe->TextureTarget->UpdateResourceImmediate(true);
        Probe->SetWorldLocation(Asset->GetBounds().Origin - FVector(Probe->OrthoWidth * 2, 0, 0));
        Probe->RegisterComponent();
        return Probe;
    };
    Capture = MakeProbe(Mesh);
    SecondCapture = MakeProbe(Follower);
    AfterTick = FWorldDelegates::OnWorldPostActorTick.AddUObject(this, &UKakudollCheckGameInstance::Inspect);
}

bool UKakudollCheckGameInstance::Measure(USceneCaptureComponent2D* Probe, double& Center)
{
    Probe->CaptureScene();
    TArray<FFloat16Color> Depth;
    if (!Probe->TextureTarget->GameThread_GetRenderTargetResource()->ReadFloat16Pixels(Depth) ||
        Depth.Num() != Side * Side) return false;
    int32 Count = 0;
    double Sum = 0;
    for (int32 I = 0; I < Depth.Num(); ++I)
    {
        const float Z = Depth[I].R.GetFloat();
        if (Z > 0 && Z < Probe->OrthoWidth * 5)
        {
            const int32 Row = I / Side;
            const int32 Col = I % Side;
            if (!Row || !Col || Row == Side - 1 || Col == Side - 1) return false;
            ++Count;
            Sum += Row;
        }
    }
    if (Count < 100 || Count > Side * Side * .95) return false;
    Center = Sum / Count;
    return true;
}

void UKakudollCheckGameInstance::Inspect(UWorld* World, ELevelTick TickType, float DeltaSeconds)
{
    if (World != GetWorld() || ++Frame < 0) return;
    struct FStep { FVector Input; float Weight; int32 LOD; float CaptureWeight; };
    static const FStep Steps[] = {
        {Back, 0, 0, 0}, {Front, 1, 0, 0}, {Oblique, .5f, 0, 1}, {Oblique, .5f, 0, 0}, {Oblique, .5f, 0, 1},
        {Front, 1, 0, .5f}, {Front, 1, 0, 0}, {Back, 0, 0, 1}, {Oblique, .5f, 0, 1}, {Front, 1, 0, 0},
        {Back, 0, 1, 0}, {Front, 1, 1, .5f}, {Oblique, .5f, 1, 1},
        {Back, 0, 2, 0}, {Front, 1, 2, .5f}, {Oblique, .5f, 2, 1},
        // 補正を有効にしたまま切り替え、最終フレームは正面のまま本体だけ解除。
        {Front, 1, 0, 0}, {Front, 1, 1, .5f}, {Front, 1, 2, 0}, {Front, 1, 0, .5f}, {Front, 0, 0, 1}
    };
    if (Frame >= UE_ARRAY_COUNT(Steps)) return;
    const FStep& Step = Steps[Frame];
    if (!Driver->IsSkinCacheAllowed() || !Secondary->IsSkinCacheAllowed())
        return Finish(false, TEXT("Compute Skin Cache unavailable"));
    auto Check = [&](const TCHAR* View, USkeletalMeshComponent* Subject, USceneCaptureComponent2D* Probe,
        float Expected, double& Neutral)
    {
        if (Subject->GetPredictedLODLevel() != Step.LOD || !Subject->MorphTargetWeights.IsValidIndex(Index) ||
            !FMath::IsNearlyEqual(Subject->MorphTargetWeights[Index], Expected))
        {
            UE_LOG(LogTemp, Error, TEXT("Kakudoll %sframe=%d LOD=%d expected LOD=%d weight=%.3f expected=%.3f"),
                View, Frame, Subject->GetPredictedLODLevel(), Step.LOD,
                Subject->MorphTargetWeights.IsValidIndex(Index) ? Subject->MorphTargetWeights[Index] : -1.f, Expected);
            return false;
        }
        double Center = 0;
        if (!Measure(Probe, Center)) return false;
        if (Neutral == 0 && Expected == 0) Neutral = Center;
        const double Pixels = Neutral - Center;
        const double Target = Side * .5 * Expected / Probe->OrthoWidth;
        UE_LOG(LogTemp, Display, TEXT("Kakudoll %sframe=%d LOD=%d weight=%.3f displacement=%.3fpx target=%.3fpx"),
            View, Frame, Step.LOD, Expected, Pixels, Target);
        if (FMath::Abs(Pixels - Target) > 1.0 || (Target > 0 && Pixels <= 0)) bMatched = false;
        return true;
    };
    if (!Check(TEXT(""), Mesh, Capture, Step.Weight, Baseline[Step.LOD]))
        return Finish(false, TEXT("main view weight, LOD or depth"));
    if (!Check(TEXT("capture "), Follower, SecondCapture, Step.CaptureWeight, SecondBaseline[Step.LOD]))
        return Finish(false, TEXT("second view weight, LOD or depth"));
    if (Frame == UE_ARRAY_COUNT(Steps) - 1)
        return Finish(bMatched, bMatched ? TEXT("all rendered frames") : TEXT("unexpected rendered displacement"));
    const FStep& Next = Steps[Frame + 1];
    if (Next.LOD != Step.LOD)
    {
        Mesh->SetForcedLOD(Next.LOD + 1);
        Follower->SetForcedLOD(Next.LOD + 1);
    }
    const FTransform Head = Mesh->GetSocketTransform(Driver->HeadSocket);
    Driver->ViewCamera->SetWorldLocation(Head.TransformPosition(Next.Input));
    const FVector Other = Next.CaptureWeight == 0 ? Back : Next.CaptureWeight == 1 ? Front : Oblique;
    Secondary->ViewCapture->SetWorldLocation(Head.TransformPosition(Other));
    if (Frame == UE_ARRAY_COUNT(Steps) - 2) Driver->Deactivate();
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
