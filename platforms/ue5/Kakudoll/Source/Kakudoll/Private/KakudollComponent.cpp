#include "KakudollComponent.h"
#include "AnimationRuntime.h"
#include "Camera/CameraComponent.h"
#include "Camera/PlayerCameraManager.h"
#include "Components/SceneCaptureComponent2D.h"
#include "Components/SkeletalMeshComponent.h"
#include "Engine/SkeletalMesh.h"
#include "Engine/SkinnedAssetCommon.h"
#include "Engine/World.h"
#include "GameFramework/Actor.h"
#include "HAL/IConsoleManager.h"
#include "Kismet/GameplayStatics.h"

DEFINE_LOG_CATEGORY_STATIC(LogKakudoll, Log, All);

UKakudollComponent::UKakudollComponent()
{
    PrimaryComponentTick.bCanEverTick = true;
    PrimaryComponentTick.TickGroup = TG_PostUpdateWork;
    bAutoActivate = true;
}

USkeletalMeshComponent* UKakudollComponent::ResolveTarget() const
{
    if (TargetMesh) return TargetMesh.Get();
    return GetOwner() ? GetOwner()->FindComponentByClass<USkeletalMeshComponent>() : nullptr;
}

bool UKakudollComponent::IsSkinCacheAllowed() const
{
    const USkeletalMeshComponent* Mesh = ResolveTarget();
    return IsValid(Mesh) && Mesh->GetSkeletalMeshAsset() &&
        Mesh->IsSkinCacheAllowed(FMath::Max(0, Mesh->GetPredictedLODLevel()));
}

static bool HasGpuMorphSettings(const USkeletalMeshComponent* Mesh)
{
    if (!IsValid(Mesh) || !IsValid(Mesh->GetSkeletalMeshAsset()) || Mesh->bDisableMorphTarget ||
        Mesh->ShouldCPUSkin() || !IsValid(Mesh->GetWorld()) || Mesh->GetWorld()->GetFeatureLevel() < ERHIFeatureLevel::SM5)
        return false;

    static const IConsoleVariable* Enable = IConsoleManager::Get().FindConsoleVariable(TEXT("r.MorphTarget.Enable"));
    static const IConsoleVariable* Mode = IConsoleManager::Get().FindConsoleVariable(TEXT("r.MorphTarget.Mode"));
    return Enable && Enable->GetInt() != 0 && Mode && Mode->GetInt() != 0;
}

bool UKakudollComponent::IsGpuMorphRenderingConfigured() const
{
    return HasGpuMorphSettings(ResolveTarget());
}

bool UKakudollComponent::TryEnableSkinCacheForTarget()
{
    USkeletalMeshComponent* Mesh = ResolveTarget();
    if (!HasGpuMorphSettings(Mesh) || !Mesh->IsRegistered() || !Mesh->GetWorld()->IsGameWorld() ||
        Mesh->IsRunningParallelEvaluation() || Mesh->GetSkeletalMeshAsset()->IsCompiling())
        return false;

    const int32 NumLODs = Mesh->GetSkeletalMeshAsset()->GetLODNum();
    if (NumLODs <= 0) return false;
    const TArray<ESkinCacheUsage> Previous = Mesh->SkinCacheUsage;
    for (int32 LODIndex = 0; LODIndex < NumLODs; ++LODIndex)
    {
        if (Mesh->IsSkinCacheAllowed(LODIndex)) continue;
        while (Mesh->SkinCacheUsage.Num() <= LODIndex) Mesh->SkinCacheUsage.Add(ESkinCacheUsage::Auto);
        Mesh->SkinCacheUsage[LODIndex] = ESkinCacheUsage::Enabled;
        // プロジェクトで無効、または Mesh Deformer が使用中の LOD は上書きできない。
        if (!Mesh->IsSkinCacheAllowed(LODIndex))
        {
            Mesh->SkinCacheUsage = Previous;
            return false;
        }
    }
    if (Previous != Mesh->SkinCacheUsage) Mesh->MarkRenderStateDirty();
    return true;
}

void UKakudollComponent::TickComponent(float DeltaTime, ELevelTick TickType, FActorComponentTickFunction* TickFunction)
{
    Super::TickComponent(DeltaTime, TickType, TickFunction);
    if (!bFollowCamera) return;
    if (IsValid(ViewCamera)) ApplyCameraPosition(ViewCamera->GetComponentLocation());
    else if (IsValid(ViewCapture)) ApplyCameraPosition(ViewCapture->GetComponentLocation());
    else if (const APlayerCameraManager* Manager = UGameplayStatics::GetPlayerCameraManager(this, 0))
        ApplyCameraPosition(Manager->GetCameraLocation());
    else ReleaseMorphs();
}

bool UKakudollComponent::ApplyCameraPosition(FVector CameraWorld)
{
    USkeletalMeshComponent* Mesh = ResolveTarget();
    double Yaw, Pitch;
    if (!IsValid(Profile) || !IsValid(Mesh) || HeadSocket.IsNone() || !Mesh->DoesSocketExist(HeadSocket) ||
        !Profile->GetViewAngles(Mesh->GetSocketTransform(HeadSocket, RTS_World), CameraWorld, Yaw, Pitch))
    {
        ReleaseMorphs();
        return false;
    }
    return ApplyTo(Mesh, Yaw, Pitch);
}

bool UKakudollComponent::ApplyAngles(double Yaw, double Pitch)
{
    return ApplyTo(ResolveTarget(), Yaw, Pitch);
}

bool UKakudollComponent::ApplyTo(USkeletalMeshComponent* Mesh, double Yaw, double Pitch)
{
    USkeletalMesh* Asset = IsValid(Mesh) ? Mesh->GetSkeletalMeshAsset() : nullptr;
    double Weights[FKakudollGrid::MaxKeys];
    if (!IsValid(Profile) || !IsValid(Asset) || !Profile->Grid.Evaluate(Yaw, Pitch, Weights))
    {
        ReleaseMorphs();
        return false;
    }
    const TArray<FName>& Names = Profile->Grid.MorphNames;
    for (FName Name : Names)
    {
        if (!Name.IsNone() && !Asset->FindMorphTarget(Name))
        {
            ReleaseMorphs();
            return false;
        }
    }

    if (Driven.Get() != Mesh) ReleaseMorphs();
    Driven = Mesh;
    // Leader Pose は本体のモーフも転送する。撮影側で無効なキーは明示的な 0 で覆う。
    const bool bOwnZero = bIndependentFollowerView && Mesh->LeaderPoseComponent.IsValid();
    // プロファイル交換で順番が変わっても、新しい値を書く前に古い割り当てを解く。
    for (int32 I = 0; I < FKakudollGrid::MaxKeys; ++I)
    {
        if (I >= Names.Num() || Slots[I].Name != Names[I] || (!bOwnZero && Weights[I] <= 0.0)) ReleaseSlot(Slots[I]);
    }
    for (int32 I = 0; I < Names.Num(); ++I)
    {
        if (Names[I].IsNone() || (!bOwnZero && Weights[I] <= 0.0)) continue;
        FOwnedMorph& Slot = Slots[I];
        const float* Current = Mesh->GetMorphTargetCurves().Find(Names[I]);
        if (Slot.Name.IsNone() || !Current || *Current != Slot.Last)
        {
            Slot.Name = Names[I];
            Slot.bHadValue = Current != nullptr;
            Slot.Previous = Current ? *Current : 0.f;
        }
        Slot.Last = static_cast<float>(Weights[I]);
        if (!Current || *Current != Slot.Last)
        {
            Mesh->SetMorphTarget(Slot.Name, Slot.Last, false);
            PendingWeights.Add(Slot.Name, Slot.Last);
        }
    }
    UpdateVisibleWeights();
    return true;
}

void UKakudollComponent::UpdateVisibleWeights()
{
    if (PendingWeights.IsEmpty()) return;
    USkeletalMeshComponent* Mesh = Driven.Get();
    USkeletalMesh* Asset = Mesh ? Mesh->GetSkeletalMeshAsset() : nullptr;
    // PostUpdateWork では通常のアニメーション評価が完了している。SetMorphTarget のみだと
    // 次の評価まで古い値が残るので、同じ UE の合成処理で変更分だけを現在の描画へ反映する。
    // 並列評価中の手動呼び出しは、エンジン側が完了時に適用する上書きだけに留める。
    if (IsValid(Asset) && Mesh->IsRegistered() && !Mesh->IsRunningParallelEvaluation() && !Asset->IsCompiling())
    {
        FAnimationRuntime::AppendActiveMorphTargets(Asset, PendingWeights,
            Mesh->ActiveMorphTargets, Mesh->MorphTargetWeights);
        Mesh->MarkRenderDynamicDataDirty();
#if !UE_BUILD_SHIPPING
        if (WarnedMesh.Get() != Mesh && GetWorld() && GetWorld()->IsGameWorld())
        {
            if (!HasGpuMorphSettings(Mesh))
            {
                WarnedMesh = Mesh;
                UE_LOG(LogKakudoll, Warning, TEXT("%s で GPU モーフが無効です。Win64 のパッケージでは補正が表示されない場合があります。Disable Morph Target、CPU Skinning、r.MorphTarget.Enable と r.MorphTarget.Mode を確認してください。"),
                    *GetNameSafe(Mesh));
            }
            else if (!Mesh->IsSkinCacheAllowed(FMath::Max(0, Mesh->GetPredictedLODLevel())))
            {
                WarnedMesh = Mesh;
                UE_LOG(LogKakudoll, Warning, TEXT("%s で Compute Skin Cache が無効です。UE 5.8 / D3D11 では各 LOD で初回のモーフ変化が 1 フレーム遅れることがあります。Support Compute Skin Cache と Skin Cache Usage を確認してください。"),
                    *GetNameSafe(Mesh));
            }
        }
#endif
    }
    PendingWeights.Reset();
}

void UKakudollComponent::ReleaseSlot(FOwnedMorph& Slot)
{
    if (Slot.Name.IsNone()) return;
    if (USkeletalMeshComponent* Mesh = Driven.Get())
    {
        const float* Current = Mesh->GetMorphTargetCurves().Find(Slot.Name);
        if (Current && *Current == Slot.Last)
        {
            Mesh->SetMorphTarget(Slot.Name, Slot.Previous, !Slot.bHadValue);
            float Weight = Slot.Previous;
            if (!Slot.bHadValue)
            {
                if (const auto* Leader = Cast<USkeletalMeshComponent>(Mesh->LeaderPoseComponent.Get()))
                    Weight = Leader->GetMorphTarget(Slot.Name);
            }
            PendingWeights.Add(Slot.Name, Weight);
        }
    }
    Slot = {};
}

void UKakudollComponent::ReleaseMorphs()
{
    for (FOwnedMorph& Slot : Slots) ReleaseSlot(Slot);
    UpdateVisibleWeights();
    Driven.Reset();
}

void UKakudollComponent::Deactivate()
{
    ReleaseMorphs();
    Super::Deactivate();
}

void UKakudollComponent::EndPlay(const EEndPlayReason::Type Reason)
{
    ReleaseMorphs();
    Super::EndPlay(Reason);
}

void UKakudollComponent::OnUnregister()
{
    ReleaseMorphs();
    Super::OnUnregister();
}
