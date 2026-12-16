#include "KakudollCheckGameInstance.h"
#include "KakudollComponent.h"
#include "Animation/MorphTarget.h"
#include "Camera/CameraComponent.h"
#include "Components/SceneCaptureComponent2D.h"
#include "Components/SkeletalMeshComponent.h"
#include "Engine/SkeletalMesh.h"
#include "Engine/SkinnedAssetCommon.h"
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
    FParse::Value(FCommandLine::Get(), TEXT("KakudollCycles="), Cycles);
    if (Cycles < 1 || Cycles > 1000) return Finish(false, TEXT("invalid cycle count"));
    USkeletalMesh* Asset = LoadObject<USkeletalMesh>(nullptr, TEXT("/Game/KakudollChecks/KD_Mesh.KD_Mesh"));
    UKakudollProfile* Profile = LoadObject<UKakudollProfile>(nullptr, TEXT("/Game/KakudollChecks/KD_Profile.KD_Profile"));
    const bool bLocal = FParse::Param(FCommandLine::Get(), TEXT("KakudollCheckLocal"));
    if (!Asset || !Profile || !Profile->Grid.IsValid() || (!bLocal && Profile->Grid.MorphNames.Num() != 1))
        return Finish(false, TEXT("missing cooked mesh or profile"));
    if (bLocal) LocalKey = Profile->Grid.MorphNames.IndexOfByPredicate([](FName Name) { return !Name.IsNone(); });
    if (bLocal && (LocalKey == INDEX_NONE || !Asset->GetSkeleton()))
        return Finish(false, TEXT("missing local morph or skeleton"));
    Morph = Profile->Grid.MorphNames[bLocal ? LocalKey : 0];
    const UMorphTarget* Target = Asset->FindMorphTargetAndIndex(Morph, Index);
    if (!Target || !Target->HasDataForLOD(0) || (!bLocal && (Asset->GetLODNum() != 3 ||
        !Target->HasDataForLOD(1) || !Target->HasDataForLOD(2))))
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
    if (bLocal)
    {
        Driver->bFollowCamera = false;
        Driver->RegisterComponent();
        for (const auto& Existing : Asset->GetMorphTargets())
        {
            if (Existing && !Profile->Grid.MorphNames.Contains(Existing->GetFName()) && Existing->HasDataForLOD(0))
            {
                LocalExpression = Existing->GetFName();
                Asset->FindMorphTargetAndIndex(LocalExpression, LocalExpressionIndex);
                Mesh->SetMorphTarget(LocalExpression, .35f);
                break;
            }
        }
    }
    else
    {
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
        Follower->SkinCacheUsage = {ESkinCacheUsage::Disabled, ESkinCacheUsage::Auto, ESkinCacheUsage::Disabled};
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

        // 撮影用だけ無効な LOD を作り、明示的な有効化で本体やアセットが変わらないことを確認する。
        const TArray<ESkinCacheUsage> MainUsage = Mesh->SkinCacheUsage;
        const TArray<ESkinCacheUsage> Before = Follower->SkinCacheUsage;
        Follower->bDisableMorphTarget = true;
        if (Secondary->IsGpuMorphRenderingConfigured() || Secondary->TryEnableSkinCacheForTarget() ||
            Follower->SkinCacheUsage != Before)
            return Finish(false, TEXT("disabled morph rendering guard"));
        Follower->bDisableMorphTarget = false;
        if (!Secondary->IsGpuMorphRenderingConfigured() || !Driver->IsSkinCacheAllowed())
        {
            if (Secondary->TryEnableSkinCacheForTarget() || Follower->SkinCacheUsage != Before ||
                Mesh->SkinCacheUsage != MainUsage)
                return Finish(false, TEXT("unsupported settings were modified"));
            return Finish(false, TEXT("GPU morph or Compute Skin Cache unavailable, settings preserved"));
        }
        if (Follower->IsSkinCacheAllowed(0) || !Follower->IsSkinCacheAllowed(1) || Follower->IsSkinCacheAllowed(2))
            return Finish(false, TEXT("skin cache test setup"));
        if (!Secondary->TryEnableSkinCacheForTarget() || !Secondary->TryEnableSkinCacheForTarget() ||
            Follower->SkinCacheUsage.Num() != 3 || Follower->SkinCacheUsage[0] != ESkinCacheUsage::Enabled ||
            Follower->SkinCacheUsage[1] != ESkinCacheUsage::Auto || Follower->SkinCacheUsage[2] != ESkinCacheUsage::Enabled ||
            Mesh->SkinCacheUsage != MainUsage)
            return Finish(false, TEXT("component skin cache override"));
        UE_LOG(LogTemp, Display, TEXT("Kakudoll skin cache override PASS"));
    }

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
        Probe->TextureTarget->InitCustomFormat(Side, Side, bLocal ? PF_A32B32G32R32F : PF_FloatRGBA, true);
        Probe->TextureTarget->UpdateResourceImmediate(true);
        Probe->SetWorldLocation(Asset->GetBounds().Origin - FVector(Probe->OrthoWidth * 2, 0, 0));
        Probe->RegisterComponent();
        return Probe;
    };
    Capture = MakeProbe(Mesh);
    if (!bLocal) SecondCapture = MakeProbe(Follower);
    AfterTick = FWorldDelegates::OnWorldPostActorTick.AddUObject(this, &UKakudollCheckGameInstance::Inspect);
}

bool UKakudollCheckGameInstance::Measure(USceneCaptureComponent2D* Probe, double& Center)
{
    Probe->CaptureScene();
    TArray<FFloat16Color> Depth;
    if (!Probe->TextureTarget->GameThread_GetRenderTargetResource()->ReadFloat16Pixels(Depth) ||
        Depth.Num() != Side * Side)
    {
        UE_LOG(LogTemp, Error, TEXT("Kakudoll depth readback failed (%d pixels)"), Depth.Num());
        return false;
    }
    int32 Count = 0;
    double Sum = 0;
    for (int32 I = 0; I < Depth.Num(); ++I)
    {
        const float Z = Depth[I].R.GetFloat();
        if (Z > 0 && Z < Probe->OrthoWidth * 5)
        {
            const int32 Row = I / Side;
            const int32 Col = I % Side;
            if (!Row || !Col || Row == Side - 1 || Col == Side - 1)
            {
                UE_LOG(LogTemp, Error, TEXT("Kakudoll subject clipped at (%d, %d)"), Col, Row);
                return false;
            }
            ++Count;
            Sum += Row;
        }
    }
    if (Count < 100 || Count > Side * Side * .95)
    {
        UE_LOG(LogTemp, Error, TEXT("Kakudoll invalid depth coverage (%d pixels)"), Count);
        return false;
    }
    Center = Sum / Count;
    return true;
}

void UKakudollCheckGameInstance::Inspect(UWorld* World, ELevelTick TickType, float DeltaSeconds)
{
    if (World != GetWorld()) return;
    // Vulkan などで初回 PSO の準備中は描画プロキシがまだ存在しない。
    // 中立姿勢の測定前だけ待つ。補正開始後は欠けたフレームを読み飛ばさない。
    if (Frame < 0)
    {
        auto Ready = [](const USkeletalMeshComponent* Subject)
        {
            return !Subject->IsPSOPrecaching() && Subject->GetSceneProxy() != nullptr;
        };
        if (!Ready(Mesh) || (Follower && !Ready(Follower)))
        {
            const double Now = FPlatformTime::Seconds();
            if (WaitingSince == 0)
            {
                WaitingSince = Now;
                UE_LOG(LogTemp, Display, TEXT("Kakudoll startup waiting for mesh PSOs and scene proxies"));
            }
            if (Now - WaitingSince > 120) return Finish(false, TEXT("mesh rendering startup timeout"));
            return;
        }
        if (WaitingSince != 0)
        {
            UE_LOG(LogTemp, Display, TEXT("Kakudoll startup ready after %.3fs"), FPlatformTime::Seconds() - WaitingSince);
            WaitingSince = 0;
        }
    }
    if (++Frame < 0) return;
    if (LocalKey != INDEX_NONE) return InspectLocal();
    struct FStep { FVector Input; float Weight; int32 LOD; float CaptureWeight; };
    static const FStep Steps[] = {
        {Back, 0, 0, 0}, {Front, 1, 0, 0}, {Oblique, .5f, 0, 1}, {Oblique, .5f, 0, 0}, {Oblique, .5f, 0, 1},
        {Front, 1, 0, .5f}, {Front, 1, 0, 0}, {Back, 0, 0, 1}, {Oblique, .5f, 0, 1}, {Front, 1, 0, 0},
        {Back, 0, 1, 0}, {Front, 1, 1, .5f}, {Oblique, .5f, 1, 1},
        {Back, 0, 2, 0}, {Front, 1, 2, .5f}, {Oblique, .5f, 2, 1},
        // 補正を有効にしたまま切り替え、最終フレームは正面のまま本体だけ解除。
        {Front, 1, 0, 0}, {Front, 1, 1, .5f}, {Front, 1, 2, 0}, {Front, 1, 0, .5f}, {Front, 0, 0, 1}
    };
    constexpr int32 Length = UE_ARRAY_COUNT(Steps);
    if (Frame >= Cycles * Length) return;
    const int32 Phase = Frame % Length;
    const FStep& Step = Steps[Phase];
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
    if (Frame == Cycles * Length - 1)
        return Finish(bMatched, bMatched ? TEXT("all rendered frames") : TEXT("unexpected rendered displacement"));
    const FStep& Next = Steps[(Phase + 1) % Length];
    if (Next.LOD != Step.LOD)
    {
        Mesh->SetForcedLOD(Next.LOD + 1);
        Follower->SetForcedLOD(Next.LOD + 1);
    }
    const FTransform Head = Mesh->GetSocketTransform(Driver->HeadSocket);
    Driver->ViewCamera->SetWorldLocation(Head.TransformPosition(Next.Input));
    const FVector Other = Next.CaptureWeight == 0 ? Back : Next.CaptureWeight == 1 ? Front : Oblique;
    Secondary->ViewCapture->SetWorldLocation(Head.TransformPosition(Other));
    if (Phase == Length - 2) Driver->Deactivate();
    // 同じメッシュ・描画リソースのまま次の周回で再び有効化する。
    if (Phase == Length - 1) Driver->Activate();
}

// 操作の直後と次のフレームで、4 方向から見た深度を比較する。画像は出力しない。
void UKakudollCheckGameInstance::InspectLocal()
{
    if (Frame > 3) return;
    const float Expected = Frame == 1 || Frame == 2 ? 1.f : 0.f;
    if (!Driver->IsSkinCacheAllowed() || !Mesh->MorphTargetWeights.IsValidIndex(Index) ||
        !FMath::IsNearlyEqual(Mesh->MorphTargetWeights[Index], Expected) ||
        (!LocalExpression.IsNone() && (Mesh->GetMorphTarget(LocalExpression) != .35f ||
            !Mesh->MorphTargetWeights.IsValidIndex(LocalExpressionIndex) ||
            !FMath::IsNearlyEqual(Mesh->MorphTargetWeights[LocalExpressionIndex], .35f))))
        return Finish(false, TEXT("local weight, expression or skin cache"));
    const FVector Center = Mesh->GetSkeletalMeshAsset()->GetBounds().Origin;
    TArray<float> Depth;
    Depth.Reserve(4 * Side * Side);
    for (FVector Direction : {FVector::ForwardVector, -FVector::ForwardVector, FVector::RightVector, -FVector::RightVector})
    {
        Capture->SetWorldLocationAndRotation(Center - Direction * (Capture->OrthoWidth * 2), Direction.Rotation());
        Capture->CaptureScene();
        TArray<FLinearColor> Pixels;
        if (!Capture->TextureTarget->GameThread_GetRenderTargetResource()->ReadLinearColorPixels(Pixels,
            FReadSurfaceDataFlags(RCM_MinMax)) || Pixels.Num() != Side * Side)
            return Finish(false, TEXT("local depth readback"));
        int32 Visible = 0;
        for (const FLinearColor& Pixel : Pixels)
        {
            const bool bForeground = Pixel.R > 0 && Pixel.R < Capture->OrthoWidth * 5;
            Visible += bForeground;
            Depth.Add(bForeground ? Pixel.R : 0.f);
        }
        if (Visible < 100 || Visible > Side * Side * .95) return Finish(false, TEXT("local coverage"));
    }
    if (Frame == 0)
    {
        NeutralDepth = MoveTemp(Depth);
        const auto& Grid = Driver->Profile->Grid;
        const double Pitch = Grid.Pitches.IsEmpty() ? 0 : Grid.Pitches[LocalKey / Grid.Yaws.Num()];
        if (!Driver->ApplyAngles(Grid.Yaws[LocalKey % Grid.Yaws.Num()], Pitch))
            return Finish(false, TEXT("local activation"));
        return;
    }
    const auto& Reference = Frame == 2 ? ActiveDepth : NeutralDepth;
    int32 Changed = 0;
    for (int32 I = 0; I < Depth.Num(); ++I) Changed += FMath::Abs(Depth[I] - Reference[I]) > .001f;
    UE_LOG(LogTemp, Display, TEXT("Kakudoll local cooked frame=%d weight=%.1f expression=%d changed_pixels=%d"),
        Frame, Expected, !LocalExpression.IsNone(), Changed);
    if ((Frame == 1) != (Changed > 0)) return Finish(false, TEXT("unexpected local depth difference"));
    if (Frame == 1) ActiveDepth = MoveTemp(Depth);
    if (Frame == 2) Driver->ReleaseMorphs();
    if (Frame == 3) Finish(true, TEXT("local correction, hold and release"));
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
