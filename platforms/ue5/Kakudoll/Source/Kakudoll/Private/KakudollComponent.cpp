#include "KakudollComponent.h"
#include "Camera/CameraComponent.h"
#include "Camera/PlayerCameraManager.h"
#include "Components/SkeletalMeshComponent.h"
#include "Engine/SkeletalMesh.h"
#include "GameFramework/Actor.h"
#include "Kismet/GameplayStatics.h"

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

void UKakudollComponent::TickComponent(float DeltaTime, ELevelTick TickType, FActorComponentTickFunction* TickFunction)
{
    Super::TickComponent(DeltaTime, TickType, TickFunction);
    if (!bFollowCamera) return;
    if (IsValid(ViewCamera)) ApplyCameraPosition(ViewCamera->GetComponentLocation());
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
    // プロファイル交換で順番が変わっても、新しい値を書く前に古い割り当てを解く。
    for (int32 I = 0; I < FKakudollGrid::MaxKeys; ++I)
    {
        if (I >= Names.Num() || Slots[I].Name != Names[I] || Weights[I] <= 0.0) ReleaseSlot(Slots[I]);
    }
    for (int32 I = 0; I < Names.Num(); ++I)
    {
        if (Names[I].IsNone() || Weights[I] <= 0.0) continue;
        FOwnedMorph& Slot = Slots[I];
        const float* Current = Mesh->GetMorphTargetCurves().Find(Names[I]);
        if (Slot.Name.IsNone() || !Current || *Current != Slot.Last)
        {
            Slot.Name = Names[I];
            Slot.bHadValue = Current != nullptr;
            Slot.Previous = Current ? *Current : 0.f;
        }
        Slot.Last = static_cast<float>(Weights[I]);
        if (!Current || *Current != Slot.Last) Mesh->SetMorphTarget(Slot.Name, Slot.Last, false);
    }
    return true;
}

void UKakudollComponent::ReleaseSlot(FOwnedMorph& Slot)
{
    if (Slot.Name.IsNone()) return;
    if (USkeletalMeshComponent* Mesh = Driven.Get())
    {
        const float* Current = Mesh->GetMorphTargetCurves().Find(Slot.Name);
        if (Current && *Current == Slot.Last) Mesh->SetMorphTarget(Slot.Name, Slot.Previous, !Slot.bHadValue);
    }
    Slot = {};
}

void UKakudollComponent::ReleaseMorphs()
{
    for (FOwnedMorph& Slot : Slots) ReleaseSlot(Slot);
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
