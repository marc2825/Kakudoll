#pragma once

#include "CoreMinimal.h"
#include "Components/ActorComponent.h"
#include "KakudollProfile.h"
#include "KakudollComponent.generated.h"

class USkeletalMeshComponent;
class UCameraComponent;

/** 1 台のカメラに対する視点依存の補正を、専用の Morph Target に適用します。 */
UCLASS(ClassGroup=(Animation), meta=(BlueprintSpawnableComponent))
class KAKUDOLL_API UKakudollComponent : public UActorComponent
{
    GENERATED_BODY()

public:
    UKakudollComponent();

    UPROPERTY(EditAnywhere, BlueprintReadWrite, Category="Kakudoll")
    TObjectPtr<UKakudollProfile> Profile;

    /** 未指定の場合は同じ Actor の最初の Skeletal Mesh を使います。 */
    UPROPERTY(EditAnywhere, BlueprintReadWrite, Category="Kakudoll")
    TObjectPtr<USkeletalMeshComponent> TargetMesh;

    /** 正面が +X、右が +Y、上が +Z になるように用意したボーンまたはソケット。 */
    UPROPERTY(EditAnywhere, BlueprintReadWrite, Category="Kakudoll")
    FName HeadSocket = TEXT("head");

    /** 未指定の場合はローカル プレイヤー 0 の最終カメラ位置を使います。 */
    UPROPERTY(EditAnywhere, BlueprintReadWrite, Category="Kakudoll")
    TObjectPtr<UCameraComponent> ViewCamera;

    /** 手動更新するときは無効にし、Apply Camera Position を呼びます。 */
    UPROPERTY(EditAnywhere, BlueprintReadWrite, Category="Kakudoll")
    bool bFollowCamera = true;

    /** ワールドのカメラ位置からボーンを参照して補正します。失敗時は補正を解除します。 */
    UFUNCTION(BlueprintCallable, Category="Kakudoll")
    bool ApplyCameraPosition(FVector CameraWorld);

    /** 角度を直接指定し、検証済みの専用 Morph Target にだけ適用します。 */
    UFUNCTION(BlueprintCallable, Category="Kakudoll")
    bool ApplyAngles(double Yaw, double Pitch);

    /** 最後に自分が書いた値だけを、上書き前の状態に戻します。 */
    UFUNCTION(BlueprintCallable, Category="Kakudoll")
    void ReleaseMorphs();

    virtual void TickComponent(float DeltaTime, ELevelTick TickType, FActorComponentTickFunction* TickFunction) override;
    virtual void Deactivate() override;
    virtual void EndPlay(const EEndPlayReason::Type Reason) override;
    virtual void OnUnregister() override;

private:
    struct FOwnedMorph
    {
        FName Name;
        float Previous = 0;
        float Last = 0;
        bool bHadValue = false;
    };

    TWeakObjectPtr<USkeletalMeshComponent> Driven;
    FOwnedMorph Slots[FKakudollGrid::MaxKeys];

    USkeletalMeshComponent* ResolveTarget() const;
    bool ApplyTo(USkeletalMeshComponent* Mesh, double Yaw, double Pitch);
    void ReleaseSlot(FOwnedMorph& Slot);
};
